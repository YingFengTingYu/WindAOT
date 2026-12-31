#include <thread>
#include <mutex>
#include <condition_variable>
#include <chrono>
#include <string>
#include <stdexcept>
#include <iostream>
int main(){ std::string result; std::mutex m; std::condition_variable cv; std::thread t([&]{std::lock_guard<std::mutex> l(m); result="ok"; cv.notify_one();}); std::unique_lock<std::mutex> l(m); if(!cv.wait_for(l,std::chrono::seconds(5),[&]{return !result.empty();})) std::abort(); l.unlock(); t.join(); try{throw std::runtime_error(result);}catch(const std::exception &e){std::cout<<e.what()<<'\n';} }
